using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.VisualBasic;
using VisualSoft.Surveillance.AVI.Api.HostedServices;

namespace VisualSoft.Surveillance.AVI.Api.Controllers
{
    [ApiController]
    [Route("api/RFID")]
    public class RFIDController : ControllerBase
    {
       
        
            private readonly AVIListnerBackgroundService _aVIListnerBackgroundService;
            //private readonly IMapper _mapper;
            public RFIDController(AVIListnerBackgroundService aVIListnerBackgroundService) //, IMapper mapper)
            {
                _aVIListnerBackgroundService = aVIListnerBackgroundService;
               // _mapper = mapper;
            }


    }
}
